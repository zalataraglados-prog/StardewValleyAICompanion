import unittest

from check_recurring_craft_inputs import project, verify


class RecurringInputProjectionTests(unittest.TestCase):
    def test_distinct_exact_outputs_with_multiple_ingredient_types(self):
        recipes = {'first': 'test 2 -4 1/Field/A 5/false/default/',
                   'same': 'test 3/Field/A/false/default/',
                   'second': 'test 1/Field/B/false/default/',
                   'machine': 'test 2/Home/C/true/default/',
                   'other': 'test 3/Home/D/false/default/',
                   'multiple': 'test 1/Field/A 1 B 1/false/default/'}
        objects = {k: {'Category': n} for k, n in [('test', 0), ('A', -19), ('B', -22), ('D', -2)]}
        outputs = project(recipes, objects)
        self.assertEqual(outputs, {('test', 0): {'A', 'B'}})
        source = '[("(O)test", 0)] = ["B", "A"],'
        self.assertEqual(verify(outputs, source), dict(inputs=1, relations=2, multi_use=1))
        for bad in (source + source, source.replace('"B"', '"A"'), source.replace('0)', '-1)'), ''):
            with self.assertRaises(ValueError):
                verify(outputs, bad)

    def test_unknown_exact_input_cannot_be_silently_omitted(self):
        with self.assertRaises(KeyError):
            project({'row': 'new 1/Field/X/false/default/'}, {'X': {'Category': -21}})
